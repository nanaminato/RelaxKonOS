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

    private static string Head(IProxyPlatformPaths paths) => Path.Combine(AuthorityDirectory(paths), "proxy-server.head");

    private static Files Capture(IProxyPlatformPaths paths)
    {
        var ledger = InboundRecordTransition.Ledger(paths);
        return new(Snapshot(ledger, MaxReceipts), Snapshot(Head(paths), MaximumIndexBytes),
            Snapshot(ledger + ".expiry", MaximumIndexBytes));
    }

    private void RequireNoCandidates(bool allowPreparedSeal = false)
    {
        if (!allowPreparedSeal && Exists(PreparedSeal(paths))) throw InvalidArchive();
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
        var source = Capture(paths);
        var current = await OpenCurrentAsync(ct) ?? throw InvalidArchive();
        await using var stream = current.Stream;
        using var reader = new StreamReader(stream);
        var raw = _protector.Unprotect(await reader.ReadToEndAsync(ct));
        var state = JsonSerializer.Deserialize<ProxyServerState>(raw, Json) ?? throw InvalidArchive();
        // A payload containing unknown or duplicate fields cannot be classified
        // as empty by projecting it onto today's model.
        if (!Empty(state) || raw != JsonSerializer.Serialize(state, Json)) return null;
        if (source.Expiry != null && await ReadIndexAsync(ct) != new ExpiryIndex(current.Digest, default)) return null;
        if (source != Capture(paths) || before != InboundRecordTransition.Source(paths)) return null;
        RequireNoCandidates();
        var review = new EmptyLedger(state.Configuration.Revision, state.Receipts.Count,
            Generation(source));
        return (review, new(new("", Guid.Empty, Guid.Empty), checked(review.Revision + 1), state.Receipts, source)
        {
            LastExpiryClaim = state.LastExpiryClaim,
            Completions = state.QueuedPublicationCompletions
        });
    }

    internal async Task<EmptyLedger?> ReviewEmptyAsync(CancellationToken ct) => (await InspectEmptyAsync(ct))?.Review;

    private byte[] ProtectRetirement(ArchiveRecord record, RetirementOwner owner)
    {
        var payload = _archiveProtector!.Protect(JsonSerializer.SerializeToUtf8Bytes(record with { Owner = owner }, Json));
        byte[] bytes = [.. ReceiptHeader, .. payload];
        if (bytes.Length > MaxReceipts) throw InvalidArchive();
        return bytes;
    }

    internal async Task<InboundRecordTransition.Pending?> PrepareRetirementAsync(EmptyLedger expected,
        RetirementOwner owner, CancellationToken ct)
    {
        if (await InspectEmptyAsync(ct) is not { } inspected || inspected.Review != expected) return null;
        var bytes = ProtectRetirement(inspected.Record, owner);
        var digest = SHA256.HashData(bytes);
        var plan = Guid.ParseExact(owner.PlanId.AsSpan(6), "N");
        return new(new(InboundRecordKind.Retirement, plan, expected.Generation,
            Convert.ToHexString(digest), Convert.ToHexString(SHA256.HashData(digest))), paths, bytes, digest);
    }

    internal static string PreparedSeal(IProxyPlatformPaths paths) => Seal(paths) + InboundRecordTransition.Prepared;

    internal static void PrepareSealDirectory(IProxyPlatformPaths paths)
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Path.GetDirectoryName(Seal(paths))!;
        RuntimeSourceStore.RequireNoLinks(directory);
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        FlushParent(directory);
    }

    private static string Generation(Files files) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files)));

    internal static bool RetirementMatches(IProxyPlatformPaths paths, InboundRecordTransition selection, bool sealedOnly)
    {
        if (HasRetirement(paths) || Exists(Head(paths) + InboundRecordTransition.Prepared)
            || Exists(InboundRecordTransition.Ledger(paths) + ".expiry.new")) return false;
        _ = InboundRecordTransition.Source(paths);
        var files = Capture(paths);
        if (files.Ledger == null || files.Head == null || Generation(files) != selection.Revision) return false;
        if (!sealedOnly) return true;
        var staged = Pinned(InboundRecordTransition.Ledger(paths) + InboundRecordTransition.Prepared, MaxReceipts);
        var digest = SHA256.HashData(staged);
        return staged.AsSpan().StartsWith(ReceiptHeader) && Convert.ToHexString(digest) == selection.LedgerDigest
            && Convert.ToHexString(SHA256.HashData(digest)) == selection.HeadDigest
            && digest.AsSpan().SequenceEqual(Pinned(PreparedSeal(paths), 32));
    }

    // The stopped coordinator has no key ring. Only the exact protected intent
    // prepared by the authorized Core can become a recoverable retirement.
    internal static bool CommitRetirement(IProxyPlatformPaths paths, InboundRecordTransition selection,
        Func<bool> approved, Action starting, CancellationToken ct)
    {
        var original = Capture(paths);
        if (Generation(original) != selection.Revision || !RetirementMatches(paths, selection, true)
            || !approved() || ct.IsCancellationRequested) return false;
        var ledger = InboundRecordTransition.Ledger(paths);
        var journal = ledger + Retiring;
        starting();
        File.Move(ledger + InboundRecordTransition.Prepared, journal);
        FlushParent(journal);
        var bytes = Pinned(journal, MaxReceipts);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != selection.LedgerDigest) throw InvalidArchive();
        FinishRetirement(paths, original, bytes, journal);
        return RetiredGeneration(paths) != null;
    }

    // The durable intent is the point of no return. After it is written,
    // recovery must be possible without the original HTTP client or its session.
    internal async Task<bool> BeginRetirementAsync(EmptyLedger expected, RetirementOwner owner, CancellationToken ct)
    {
        if (await InspectEmptyAsync(ct) is not { } inspected || inspected.Review != expected) return false;
        var bytes = ProtectRetirement(inspected.Record, owner);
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
        RequireNoCandidates(allowPreparedSeal: true);
        if (Exists(Archive(paths)) || Exists(Journal + ".new")) throw InvalidArchive();
        var bytes = Pinned(Journal, MaxReceipts);
        var record = Unseal(bytes);
        if (!Exists(Seal(paths)) && !Exists(PreparedSeal(paths)))
        {
            if (Capture(paths) != record.Source) throw InvalidArchive();
            PrepareSealDirectory(paths);
            await WriteAtomicAsync(Seal(paths), SHA256.HashData(bytes), ct);
        }
        FinishRetirement(paths, record.Source, bytes, Journal);
    }

    private static void FinishRetirement(IProxyPlatformPaths paths, Files original, byte[] bytes, string journal)
    {
        var digest = SHA256.HashData(bytes);
        var seal = Seal(paths);
        var now = Capture(paths);
        // Only a prefix of expiry -> ledger -> authority can have completed.
        if (now != original && now != (original with { Expiry = null }) &&
            now != new Files(null, original.Head, null) && now != new Files(null, null, null)) throw InvalidArchive();
        if (Exists(PreparedSeal(paths)))
        {
            if (now != original || Exists(seal) || !digest.AsSpan().SequenceEqual(Pinned(PreparedSeal(paths), 32)))
                throw InvalidArchive();
            File.Move(PreparedSeal(paths), seal);
            FlushParent(seal);
        }
        if (!digest.AsSpan().SequenceEqual(Pinned(seal, 32)) || Exists(seal + ".new")) throw InvalidArchive();
        void Finish(string path, string? expected, int maximum)
        {
            if (Snapshot(path, maximum) != expected) throw InvalidArchive();
            if (expected != null) Remove(path);
        }
        var ledger = InboundRecordTransition.Ledger(paths);
        Finish(ledger + ".expiry", now.Expiry, MaximumIndexBytes);
        Finish(ledger, now.Ledger, MaxReceipts);
        Finish(Head(paths), now.Head, MaximumIndexBytes);
        if (Capture(paths) != new Files(null, null, null) || !bytes.AsSpan().SequenceEqual(Pinned(journal, MaxReceipts)))
            throw InvalidArchive();
        File.Move(journal, Archive(paths));
        FlushParent(journal);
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
