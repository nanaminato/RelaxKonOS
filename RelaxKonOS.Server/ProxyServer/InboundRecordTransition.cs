using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Proxy;

namespace RelaxKonOS.Server.ProxyServer;

internal enum InboundRecordKind { Credential = 1, Principal = 2, Subscription = 3, Draft = 4, Retirement = 5 }

// Only the service identity can decrypt or issue a ledger. Keep the next head
// outside the state backup just like the active head. Neither file goes into SQLite.
internal sealed record InboundRecordTransition(InboundRecordKind Kind, Guid RecordId, string Revision, string LedgerDigest, string HeadDigest)
{
    private const int MaxLedger = 16 * 1024 * 1024;
    private const int MaxHead = 4096;
    internal const string Prepared = ".uninstall";
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string State(IProxyPlatformPaths paths) => ProxyServerStore.StateDirectory(paths);
    internal static string Ledger(IProxyPlatformPaths paths) => Path.Combine(State(paths), "proxy-server.protected");
    private static string Head(IProxyPlatformPaths paths) => Path.Combine(ProxyServerStore.AuthorityDirectory(paths), "proxy-server.head");
    private static PinnedDirectoryReader Reader(IProxyPlatformPaths paths) =>
        new(new[] { paths.GetStateDirectory(), ProxyServerStore.AuthorityDirectory(paths) }.Distinct());

    private static void Absent(string path)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        try { File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        throw new InvalidDataException("Unsettled inbound transition.");
    }

    internal static string Source(IProxyPlatformPaths paths, bool staged = false)
    {
        var reader = Reader(paths);
        var ledger = Ledger(paths);
        var head = Head(paths);
        var operations = Path.Combine(paths.GetStateDirectory(), ProxyOperationStore.LedgerFileName);
        Absent(operations + ".new");
        if (!staged) Absent(ledger + ".staged");
        Absent(ledger + ".staged.new");
        Absent(head + ".new");
        var present = true;
        try { File.GetAttributes(operations); }
        catch (FileNotFoundException) { present = false; }
        if (present)
        {
            var entries = reader.ReadPinned(operations, ProxyOperationStore.MaximumLedgerBytes);
            if (!ProxyOperationStore.SettledForPurge(entries.Bytes)) throw new InvalidDataException("Proxy operations still active.");
        }
        return Generation(paths);
    }

    // The platform uninstaller has no key ring. Bind the encrypted generation
    // examined by Core, including the absence of any previous publication.
    internal static string EmptyGeneration { get; } = Hash("no-inbound"u8.ToArray());

    internal static string Generation(IProxyPlatformPaths paths)
    {
        if (!ProxyServerStore.HasPublicationFiles(paths)) return EmptyGeneration;
        if (ProxyServerStore.RetiredGeneration(paths) is { } archive) return archive;
        var ledger = Ledger(paths);
        var head = Head(paths);
        var reader = Reader(paths);
        string Bind(string path, int maximum)
        {
            var stamp = reader.Identify(path);
            return stamp + reader.Digest(path, stamp, maximum);
        }
        return Hash(Encoding.UTF8.GetBytes(Bind(ledger, MaxLedger) + Bind(head, MaxHead)));
    }

    internal static bool Settled(ProxyServerState state) =>
        state.PendingPublication == null && state.PendingPublicationOperationId == null && state.PendingPreviousHash == null &&
        !state.PendingRollback && !state.PendingQueuedPublication;

    internal sealed record DraftSelection(ProxyServerInbound Inbound, bool RemovesKey, string Revision);
    private static readonly byte[] DraftReviewKey = RandomNumberGenerator.GetBytes(32);

    internal static DraftSelection? EligibleDraft(ProxyServerState state, Guid id)
    {
        var config = state.Configuration;
        if (id == Guid.Empty || !Settled(state) || !SingBoxConfiguration.Validate(config).Valid ||
            config.Revision == long.MaxValue ||
            config.Inbounds.SingleOrDefault(i => i.Id == id) is not { Enabled: false } draft ||
            state.Credentials.Any(c => c.InboundIds.Contains(id))) return null;

        // A protocol change may have left a REALITY key attached to a different kind of draft.
        var keys = state.Keys.Where(k => k.InboundId == id).ToArray();
        if (keys.Length > 1 || draft.Protocol == ProxyServerProtocol.VlessReality && keys.Length != 1) return null;
        var key = keys.SingleOrDefault();
        bool Related(ProxyServerRealityKey other) => other.InboundId == id ||
            key != null && (other.PrivateKey == key.PrivateKey || other.PublicKey == key.PublicKey);
        bool Referenced(ProxyServerMaterial? material) => material != null &&
            (material.Configuration.Inbounds.Any(i => i.Id == id) || material.Keys.Any(Related) ||
             material.Credentials.Any(c => c.InboundIds.Contains(id)) ||
             material.Certificates?.Any(c => c.InboundId == id) == true);
        if (state.Keys.Any(k => k.InboundId != id && Related(k)) ||
            Referenced(state.Published) || Referenced(state.PreviousPublished)) return null;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { id, config, key });
        try { return new(draft, key != null, Convert.ToHexString(HMACSHA256.HashData(DraftReviewKey, bytes))); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static StoredSubscription? EligibleSubscription(ProxyServerState state, Guid id)
    {
        if (id == Guid.Empty || !Settled(state) ||
            state.Subscriptions.Where(s => s.Id == id).ToArray() is not [{ Revoked: true } row] ||
            state.Subscriptions.Any(s => s.Id != id && s.TokenHash == row.TokenHash)) return null;
        return row;
    }

    internal static StoredPrincipal? EligiblePrincipal(ProxyServerState state, Guid id)
    {
        if (id == Guid.Empty || !Settled(state) || state.Credentials.Any(c => c.PrincipalId == id)) return null;
        return state.Principals.Where(p => p.Id == id).ToArray() is [var principal] ? principal : null;
    }

    internal static StoredCredential? Eligible(ProxyServerState state, Guid id)
    {
        if (id == Guid.Empty || state.Credentials.Where(c => c.Id == id).ToArray() is not [{ Enabled: false } credential] ||
            !Settled(state) ||
            state.Published?.Credentials.Any(c => c.Id == id || c.Value == credential.Value) == true ||
            state.PreviousPublished?.Credentials.Any(c => c.Id == id || c.Value == credential.Value) == true ||
            state.Credentials.Any(c => c.Id != id && c.Value == credential.Value) ||
            state.Subscriptions.Any(s => s.CredentialId == id && !s.Revoked)) return null;
        return credential;
    }

    // Called under the publication gate. Build one complete successor for this ledger generation.
    internal static async Task<Pending?> PrepareAsync(ProxyServerStore store, InboundRecordKind kind, Guid id,
        string reviewed, CancellationToken ct)
    {
        var paths = store.PlatformPaths;
        var before = Source(paths);
        var state = await store.ReadAsync(ct);
        ProxyServerState next;
        switch (kind)
        {
            case InboundRecordKind.Credential:
                if (Eligible(state, id) is not { } credential ||
                    reviewed != ProxyServerService.RemovalRevision(state, credential, state.Subscriptions.Where(s => s.CredentialId == id)))
                    return null;
                next = state with { Credentials = state.Credentials.Where(c => c.Id != id).ToArray() };
                break;
            case InboundRecordKind.Draft:
                if (EligibleDraft(state, id) is not { } draft || reviewed != draft.Revision) return null;
                next = state with
                {
                    Configuration = state.Configuration with
                    {
                        Revision = checked(state.Configuration.Revision + 1),
                        Inbounds = state.Configuration.Inbounds.Where(i => i.Id != id).ToArray()
                    },
                    Keys = state.Keys.Where(k => k.InboundId != id).ToArray()
                };
                break;
            case InboundRecordKind.Subscription:
                if (EligibleSubscription(state, id) is not { } subscription ||
                    reviewed != ProxyServerService.SubscriptionRevision(subscription)) return null;
                next = state with { Subscriptions = state.Subscriptions.Where(s => s.Id != id).ToArray() };
                break;
            case InboundRecordKind.Principal:
                if (EligiblePrincipal(state, id) is not { } principal ||
                    reviewed != ProxyServerService.PrincipalRevision(principal, [])) return null;
                next = state with { Principals = state.Principals.Where(p => p.Id != id).ToArray() };
                break;
            default:
                return null;
        }
        if (Source(paths) != before) return null;
        var (ledger, head) = store.ProtectTransition(next);
        if (ledger.Length > MaxLedger || head.Length > MaxHead) return null;
        return new(new(kind, id, before, Hash(ledger), Hash(head)), paths, ledger, head);
    }

    internal sealed class Pending(InboundRecordTransition selection, IProxyPlatformPaths paths, byte[] ledger, byte[] head)
    {
        internal InboundRecordTransition Selection => selection;
        internal IProxyPlatformPaths Paths => paths;

        // Until a normal host drain the candidate exists only in memory.
        internal async Task<bool> SealAsync(CancellationToken ct)
        {
            var gate = new ProxyPublicationGate(paths);
            await gate.WaitAsync(ct);
            try
            {
                if (!Selection.Matches(paths, false)) return false;
                Discard(paths);
                await CreateAsync(Ledger(paths) + Prepared, ledger, ct);
                if (Selection.Kind == InboundRecordKind.Retirement)
                {
                    ProxyServerStore.PrepareSealDirectory(paths);
                    await CreateAsync(ProxyServerStore.PreparedSeal(paths), head, ct);
                }
                else await CreateAsync(Head(paths) + Prepared, head, ct);
                return Selection.Matches(paths, true);
            }
            finally { gate.Release(); }
        }

        private static async Task CreateAsync(string path, byte[] bytes, CancellationToken ct)
        {
            RuntimeSourceStore.RequireNoLinks(path);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var file = new FileStream(path, options);
            await file.WriteAsync(bytes, ct);
            file.Flush(true);
            Sync(path);
        }
    }

    // A later ordinary write invalidates any handoff left by a cancelled uninstall.
    internal static void Discard(IProxyPlatformPaths paths)
    {
        foreach (var path in new[] { Head(paths) + Prepared, Ledger(paths) + Prepared, ProxyServerStore.PreparedSeal(paths) })
        {
            RuntimeSourceStore.RequireNoLinks(path);
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void Sync(string path)
    {
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
    }

    private static bool DigestMatches(IProxyPlatformPaths paths, string file, int limit, string digest)
    {
        var reader = Reader(paths);
        return reader.Digest(file, reader.Identify(file), limit) == digest;
    }

    internal bool Matches(IProxyPlatformPaths paths, bool sealedOnly) =>
        Kind == InboundRecordKind.Retirement ? ProxyServerStore.RetirementMatches(paths, this, sealedOnly) :
        Source(paths) == Revision && (!sealedOnly ||
            DigestMatches(paths, Ledger(paths) + Prepared, MaxLedger, LedgerDigest) &&
            DigestMatches(paths, Head(paths) + Prepared, MaxHead, HeadDigest));

    // The offline coordinator never opens a key ring. Commit at the same
    // head rename as WriteAsync. OpenCurrentAsync recovers a lost final promotion.
    internal bool Commit(IProxyPlatformPaths paths, Func<bool> approved, Action starting, CancellationToken ct)
    {
        var gate = new ProxyPublicationGate(paths);
        gate.WaitAsync(ct).GetAwaiter().GetResult();
        try
        {
            if (Kind == InboundRecordKind.Retirement)
                return ProxyServerStore.CommitRetirement(paths, this, approved, starting, ct);
            var ledger = Ledger(paths);
            var head = Head(paths);
            var staged = ledger + ".staged";
            if (!Matches(paths, true) || !approved() || ct.IsCancellationRequested) return false;
            File.Move(ledger + Prepared, staged);
            var ready = false;
            try
            {
                Sync(staged);
                if (Source(paths, staged: true) != Revision || !DigestMatches(paths, staged, MaxLedger, LedgerDigest) ||
                    !DigestMatches(paths, head + Prepared, MaxHead, HeadDigest) || !approved() || ct.IsCancellationRequested)
                    return false;
                starting();
                ready = true;
            }
            finally
            {
                if (!ready) File.Move(staged, ledger + Prepared);
            }
            File.Move(head + Prepared, head, true);
            Sync(head);
            File.Move(staged, ledger, true);
            Sync(ledger);
            return DigestMatches(paths, ledger, MaxLedger, LedgerDigest) && DigestMatches(paths, head, MaxHead, HeadDigest);
        }
        finally { gate.Release(); }
    }
}
