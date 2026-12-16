using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.ServerModule.Tunnels.Contracts;

namespace RelaxKonOS.Server.Tunnels;

internal enum FrpcCommitState { NotSubmitted, Unknown, Published, Restored }
internal enum FrpcPublishOutcome { Denied, Conflict, Invalid, Verified, Compensated, Reconcile }
internal sealed record FrpcPublishResult(FrpcCommitState Commit, FrpcPublishOutcome Outcome);

internal sealed record FrpcTrafficRequest(Guid Nonce, FrpcTarget Target, string Revision);

// A trusted probe correlates a fresh request at the target tunnel and controlled origin.
// Process liveness or log lines alone cannot prove end-to-end tunnel connectivity.
internal sealed record FrpcTrafficEvidence(FrpcTrafficRequest Request, bool ProxyWitness, bool OriginWitness)
{
    internal bool Matches(FrpcTrafficRequest expected) =>
        Request == expected && ProxyWitness && OriginWitness;
}

internal sealed record FrpcActiveFile(string Identity, string Revision, byte[] Bytes)
{
    public override string ToString() => "Private frpc active file";
}

// Host-side encrypted recovery journal independent of the platform SQLite ledger.
internal sealed class FrpcRecoveryJournal : IDisposable
{
    internal sealed record IntentRecord(Guid OperationId, string Scope, FrpcTarget Target,
        string ExpectedRevision, string CandidateHash);
    internal sealed record Image(IntentRecord Intent, FrpcActiveFile Original)
    {
        public override string ToString() => "Frpc recovery image";
    }
    private sealed record Receipt(IntentRecord Intent, FrpcPublishResult Result);

    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private const string Pending = "pending";
    private const int Limit = 4 * 1024 * 1024;
    private readonly string root;
    private readonly Action verifyRoot;
    private readonly AesGcm cipher;

    internal FrpcRecoveryJournal(string root, ReadOnlySpan<byte> key, Action verifyRoot)
    {
        if (key.Length != 32) throw new ArgumentException(nameof(key));
        this.root = root;
        this.verifyRoot = verifyRoot;
        cipher = new(key, 16);
    }

    public void Dispose() => cipher.Dispose();
    private static string Final(Guid id) => $"{id:N}.receipt";
    private static byte[] Context(string name) => Encoding.ASCII.GetBytes("RelaxKonOS/Frpc/publish/v1/" + name);

    private void Create<T>(string name, T value)
    {
        verifyRoot();
        var plain = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        try
        {
            if (plain.Length > Limit) throw new IOException();
            var bytes = new byte[28 + plain.Length];
            RandomNumberGenerator.Fill(bytes.AsSpan(0, 12));
            cipher.Encrypt(bytes.AsSpan(0, 12), plain, bytes.AsSpan(28), bytes.AsSpan(12, 16), Context(name));
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(Path.Combine(root, name), options))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            verifyRoot();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private T? Read<T>(string name) where T : class
    {
        verifyRoot();
        var path = Path.Combine(root, name);
        FileStream file;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (FileNotFoundException) { verifyRoot(); return null; }
        using (file)
        {
            if (file.Length is <= 28 or > Limit + 28) throw new IOException();
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new IOException();
            var plain = new byte[bytes.Length - 28];
            try
            {
                cipher.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(28), bytes.AsSpan(12, 16), plain, Context(name));
                verifyRoot();
                return JsonSerializer.Deserialize<T>(plain, Json) ?? throw new IOException();
            }
            catch (Exception e) when (e is CryptographicException or JsonException) { throw new IOException(); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    internal FrpcPublishResult? Lookup(IntentRecord intent)
    {
        var unknown = new FrpcPublishResult(FrpcCommitState.Unknown, FrpcPublishOutcome.Reconcile);
        try
        {
            var receipt = Read<Receipt>(Final(intent.OperationId));
            if (receipt != null) return receipt.Intent == intent ? receipt.Result : unknown;
            return Read<Image>(Pending) == null ? null : unknown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return unknown; }
    }

    internal FrpcPublishResult Query(string scope, Guid operationId)
    {
        try
        {
            if (Read<Receipt>(Final(operationId)) is { } receipt &&
                receipt.Intent.OperationId == operationId && receipt.Intent.Scope == scope)
                return receipt.Result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(FrpcCommitState.Unknown, FrpcPublishOutcome.Reconcile);
    }

    internal Image? Recovery(IntentRecord intent) =>
        Read<Image>(Pending) is { } image && image.Intent == intent ? image : null;

    internal void Begin(IntentRecord intent, FrpcActiveFile original)
    {
        if (Lookup(intent) != null || string.IsNullOrEmpty(original.Identity) ||
            original.Revision != intent.ExpectedRevision || original.Bytes.Length == 0)
            throw new IOException();
        Create(Pending, new Image(intent, original));
        if (Recovery(intent) is not { } saved || saved.Original.Identity != original.Identity ||
            saved.Original.Revision != original.Revision ||
            !saved.Original.Bytes.AsSpan().SequenceEqual(original.Bytes))
            throw new IOException();
    }

    internal void Finish(IntentRecord intent, FrpcPublishResult result)
    {
        if (result is not ((FrpcCommitState.Published, FrpcPublishOutcome.Verified)
            or (FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Conflict or FrpcPublishOutcome.Denied or FrpcPublishOutcome.Invalid)
            or (FrpcCommitState.Restored, FrpcPublishOutcome.Compensated)) ||
            Recovery(intent) == null)
            throw new IOException();
        Create(Final(intent.OperationId), new Receipt(intent, result));
        File.Delete(Path.Combine(root, Pending));
        verifyRoot();
    }
}

// Host owns the per-target/draft execution lease, independent recovery journal, native config
// validation, conditional atomic file replacement, service reload and controlled traffic probe.
internal interface IFrpcPublicationHost
{
    Task<IDisposable> AcquireAsync(FrpcTarget target, Guid profileId, CancellationToken ct);
    FrpcRecoveryJournal OpenJournal(FrpcTarget target);
    Task<FrpcActiveFile?> ReadActiveAsync(FrpcTarget target, CancellationToken ct);
    Task<bool> ValidateCandidateAsync(FrpcTarget target, ReadOnlyMemory<byte> candidate, CancellationToken ct);
    Task<FrpcActiveFile?> ReplaceAsync(FrpcTarget target, FrpcActiveFile expected, ReadOnlyMemory<byte> content,
        Func<Task<bool>> current);
    Task<bool> ReloadAsync(FrpcTarget target, CancellationToken ct);
    Task<FrpcTrafficEvidence?> ProbeTrafficAsync(FrpcTrafficRequest request, CancellationToken ct);
}

internal sealed class FrpcPublicationTransaction(
    FrpcAccessStore store,
    FrpcObserver observer,
    DataProtectionSecretStore secrets,
    ITunnelExecution module,
    IFrpcPublicationHost host,
    TimeProvider clock)
{
    private static readonly FrpcPublishResult Denied = new(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Denied);
    private static readonly FrpcPublishResult Conflict = new(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Conflict);
    private static readonly FrpcPublishResult Invalid = new(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Invalid);

    internal static string ScopeKey(ObservationScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.AppId
        })));

    internal async Task<FrpcPublishResult?> QueryAsync(ObservationScope scope, Guid operationId,
        Func<CancellationToken, Task<bool>> permitted, CancellationToken ct)
    {
        if (operationId == Guid.Empty || !await permitted(ct)) return null;
        var entry = await store.PublicationByIdAsync(scope, operationId, ct);
        if (entry == null) return null;
        if (entry.State is "Verified") return new(FrpcCommitState.Published, FrpcPublishOutcome.Verified);
        if (entry.State is "Restored") return new(FrpcCommitState.Restored, FrpcPublishOutcome.Compensated);
        if (entry.State is "Rejected") return new(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Conflict);
        if (entry.State is "Ready") return new(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Conflict);
        using var journal = host.OpenJournal(new((FrpcOwner)entry.Owner, entry.Service));
        var receipt = journal.Query(ScopeKey(scope), operationId);
        return receipt.Outcome == FrpcPublishOutcome.Reconcile
            ? new(FrpcCommitState.Unknown, FrpcPublishOutcome.Reconcile)
            : receipt;
    }

    internal async Task<FrpcPublishResult> ApplyAsync(ObservationScope scope, FrpcPublishReview review,
        Func<CancellationToken, Task<bool>> permitted, CancellationToken ct)
    {
        var state = FrpcCommitState.NotSubmitted;
        var claimed = false;
        var journalStarted = false;
        try
        {
            if (review.OperationId == Guid.Empty || !await permitted(ct)) return Denied;
            var entry = await store.PublicationAsync(scope, review, ct);
            if (entry == null) return Denied;
            var target = new FrpcTarget((FrpcOwner)entry.Owner, entry.Service);
            if (entry.State == "Verified") return new(FrpcCommitState.Published, FrpcPublishOutcome.Verified);
            if (entry.State == "Restored") return new(FrpcCommitState.Restored, FrpcPublishOutcome.Compensated);
            if (entry.State == "Rejected") return Conflict;
            if (entry.State == "Pending")
            {
                using var existingJournal = host.OpenJournal(target);
                return existingJournal.Query(ScopeKey(scope), review.OperationId);
            }

            using var lease = await host.AcquireAsync(target, entry.ProfileId, ct);
            using var journal = host.OpenJournal(target);
            using var prepared = await store.PreparePublishAsync(scope, review.Intent, review, observer, secrets, module, permitted, ct);
            if (prepared == null) return await permitted(ct) ? Conflict : Denied;

            var original = await host.ReadActiveAsync(target, ct);
            if (original == null || string.IsNullOrEmpty(original.Identity) ||
                original.Revision != Convert.ToHexString(SHA256.HashData(original.Bytes)))
                return Conflict;

            var candidateHash = Convert.ToHexString(SHA256.HashData(prepared.Content.Span));
            var record = new FrpcRecoveryJournal.IntentRecord(review.OperationId, ScopeKey(scope), target,
                original.Revision, candidateHash);
            if (journal.Lookup(record) is { } previous) return previous;

            if (!await store.ClaimAsync(scope, review, entry, ct)) return Conflict;
            claimed = true;

            async Task<FrpcPublishResult> CompleteLedgerAsync(FrpcPublishResult result, FrpcPublicationState ledgerState)
            {
                try
                {
                    await store.CompleteAsync(scope, review, ledgerState);
                    return result;
                }
                catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                {
                    return new(result.Commit, FrpcPublishOutcome.Reconcile);
                }
            }

            if (!await host.ValidateCandidateAsync(target, prepared.Content, ct))
                return await CompleteLedgerAsync(Invalid, FrpcPublicationState.Rejected);

            var revoked = false;
            async Task<bool> Current()
            {
                if (ct.IsCancellationRequested || review.ExpiresAt <= clock.GetUtcNow()) return false;
                var live = await host.ReadActiveAsync(target, ct);
                if (live == null || live.Identity != original.Identity || live.Revision != original.Revision ||
                    !live.Bytes.AsSpan().SequenceEqual(original.Bytes)) return false;
                if (journalStarted && journal.Recovery(record) == null) return false;
                var currentGrant = await store.AuthorizeAsync(scope, target, ct);
                revoked = currentGrant == null || currentGrant.Generation != entry.Generation || !await permitted(ct);
                if (revoked) return false;
                var observed = await observer.ReadAsync(scope, target, store.AuthorizeAsync, review.Intent.InstanceRef[64..], ct);
                return observed?.Instance.Revision == review.Intent.Revision;
            }

            if (!await Current())
                return await CompleteLedgerAsync(revoked ? Denied : Conflict, FrpcPublicationState.Rejected);
            ct.ThrowIfCancellationRequested();

            journalStarted = true;
            journal.Begin(record, original);
            state = FrpcCommitState.Unknown;

            var written = await host.ReplaceAsync(target, original, prepared.Content, Current);
            if (written == null)
            {
                state = FrpcCommitState.NotSubmitted;
                var outcome = revoked ? FrpcPublishOutcome.Denied : FrpcPublishOutcome.Conflict;
                var notSwitched = new FrpcPublishResult(state, outcome);
                journal.Finish(record, notSwitched);
                return await CompleteLedgerAsync(notSwitched, FrpcPublicationState.Rejected);
            }

            // Disconnects must not interrupt post-switch verification or guarded compensation.
            state = FrpcCommitState.Published;

            async Task<bool> MatchesAsync(FrpcActiveFile expected, ReadOnlyMemory<byte> expectedBytes)
            {
                if (!expected.Bytes.AsSpan().SequenceEqual(expectedBytes.Span)) return false;
                var live = await host.ReadActiveAsync(target, CancellationToken.None);
                return live != null && live.Identity == expected.Identity && live.Revision == expected.Revision &&
                    live.Bytes.AsSpan().SequenceEqual(expectedBytes.Span);
            }

            async Task<bool> VerifyAsync(FrpcActiveFile file, ReadOnlyMemory<byte> expectedBytes)
            {
                if (!await MatchesAsync(file, expectedBytes)) return false;
                if (!await host.ReloadAsync(target, CancellationToken.None)) return false;
                if (!await MatchesAsync(file, expectedBytes)) return false;
                var probe = new FrpcTrafficRequest(Guid.NewGuid(), target, file.Revision);
                var evidence = await host.ProbeTrafficAsync(probe, CancellationToken.None);
                return evidence != null && evidence.Matches(probe) && await MatchesAsync(file, expectedBytes);
            }

            bool verified;
            try { verified = await VerifyAsync(written, prepared.Content); }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException)
            { verified = false; }

            if (verified)
            {
                var ok = new FrpcPublishResult(FrpcCommitState.Published, FrpcPublishOutcome.Verified);
                journal.Finish(record, ok);
                return await CompleteLedgerAsync(ok, FrpcPublicationState.Verified);
            }

            // Guarded compensation: never overwrite an external modification.
            if (!await MatchesAsync(written, prepared.Content))
                return new(state, FrpcPublishOutcome.Reconcile);

            state = FrpcCommitState.Unknown;
            var restored = await host.ReplaceAsync(target, written, original.Bytes,
                async () => journal.Recovery(record) != null && await MatchesAsync(written, prepared.Content));
            if (restored == null)
                return new(FrpcCommitState.Published, FrpcPublishOutcome.Reconcile);

            state = FrpcCommitState.Restored;
            bool restoredOk;
            try { restoredOk = await VerifyAsync(restored, original.Bytes); }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException)
            { restoredOk = false; }

            if (!restoredOk)
                return new(state, FrpcPublishOutcome.Reconcile);

            var compensated = new FrpcPublishResult(FrpcCommitState.Restored, FrpcPublishOutcome.Compensated);
            journal.Finish(record, compensated);
            return await CompleteLedgerAsync(compensated, FrpcPublicationState.Restored);
        }
        catch (OperationCanceledException) when (!journalStarted && ct.IsCancellationRequested)
        {
            if (claimed)
            {
                try { await store.CompleteAsync(scope, review, FrpcPublicationState.Rejected); }
                catch { }
            }
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
            OperationCanceledException or TimeoutException or JsonException)
        {
            return journalStarted ? new(state, FrpcPublishOutcome.Reconcile) : Invalid;
        }
    }
}
