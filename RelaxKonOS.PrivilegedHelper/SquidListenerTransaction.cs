using System.Security.Cryptography;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.PrivilegedHelper;

internal enum SquidTrial { Allow, Deny, Challenge }
internal sealed record SquidPublishIntent(Guid OperationId, string Scope, SquidListenerCheck Check,
    string CandidateHash, DateTimeOffset ExpiresAt);
internal sealed record SquidTrialRequest(Guid Nonce, string Instance, int Port, SquidTrial Trial);

// A trusted probe correlates a fresh request at the selected proxy and the controlled origin.
// An HTTP status alone cannot distinguish a direct connection or an upstream denial.
internal sealed record SquidTrialEvidence(SquidTrialRequest Request, int Status, bool ProxyWitness,
    bool? OriginWitness, bool ProxyAuthenticationChallenge)
{
    internal bool Matches(SquidTrialRequest expected) => Request == expected && ProxyWitness && expected.Trial switch
    {
        SquidTrial.Allow => Status == 200 && OriginWitness == true && !ProxyAuthenticationChallenge,
        SquidTrial.Deny => Status == 403 && OriginWitness == false && !ProxyAuthenticationChallenge,
        SquidTrial.Challenge => Status == 407 && OriginWitness == false && ProxyAuthenticationChallenge,
        _ => false
    };
}

// The host owns the shared publication/account/lifecycle lock, scoped durable recovery and fixed probe targets.
// Lookup returns null only for a positively verified fresh operation. Missing or ambiguous history must block.
// Replace must preserve security attributes, check the exact expected inode and call current immediately
// before switching. Null means definitely not switched. Return the staged file identity, never a later read.
internal interface ISquidListenerHost
{
    Task<IDisposable> AcquireAsync(CancellationToken ct);
    SquidListenerJournal OpenJournal();
    Task<bool> AuthorizedAsync(SquidPublishIntent intent, CancellationToken ct);
    Task<bool> ReadyAsync(SquidPublishIntent intent, CancellationToken ct);
    Task<SquidObservation> ObserveAsync(CancellationToken ct);
    Task<SquidParseOutcome> ParseAsync(SquidValidationTree tree, CancellationToken ct);
    Task<SquidSourceFile?> ReplaceAsync(SquidSourceFile expected, ReadOnlyMemory<byte> content, Func<Task<bool>> current);
    Task<bool> ValidateActiveAsync(SquidInstance instance);
    Task<bool> ReloadAsync(SquidInstance instance);
    Task<SquidTrialEvidence?> ProbeAsync(SquidTrialRequest request, CancellationToken ct);
}

internal sealed class SquidListenerTransaction(ISquidListenerHost host, TimeProvider clock)
{
    private static readonly SquidPublishResult Denied = new(SquidCommitState.NotSubmitted, SquidPublishOutcome.Denied);
    private static readonly SquidPublishResult Conflict = new(SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict);
    private static readonly SquidPublishResult Invalid = new(SquidCommitState.NotSubmitted, SquidPublishOutcome.Invalid);

    internal async Task<SquidPublishResult> ApplyAsync(SquidPublishIntent intent, CancellationToken ct, bool reserve = false)
    {
        var state = SquidCommitState.NotSubmitted;
        var journalStarted = false;
        try
        {
            intent.Check.OnDeserialized();
            if (intent.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(intent.Scope) ||
                intent.CandidateHash is not { Length: 64 } || !intent.CandidateHash.All(char.IsAsciiHexDigitUpper)) return Invalid;
            using var lease = await host.AcquireAsync(ct);
            if (!await host.AuthorizedAsync(intent, ct)) return Denied;
            using var journal = host.OpenJournal();
            if (reserve && intent.ExpiresAt > clock.GetUtcNow())
            {
                try { journal.Prepare(intent); }
                catch (IOException) { return new(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile); }
            }
            if (journal.Lookup(intent) is { } previous) return previous;
            SquidPublishResult Reject(SquidPublishResult result) => journal.Refuse(intent, result);
            SquidPublishResult Finish(SquidPublishOutcome outcome)
            {
                var result = new SquidPublishResult(state, outcome);
                journal.Finish(intent, result);
                return result;
            }
            if (intent.ExpiresAt <= clock.GetUtcNow() || !await host.ReadyAsync(intent, ct)) return Reject(Conflict);

            var before = await host.ObserveAsync(ct);
            var check = intent.Check;
            var tree = await SquidValidationTree.BuildAsync(before, check.Instance, check.Revision, check.Order, check.DesiredPort, ct);
            if (tree == null || tree.CandidateHash != intent.CandidateHash) return Reject(Conflict);
            if (await host.ParseAsync(tree, ct) != SquidParseOutcome.Accepted) return Reject(Invalid);
            var patch = await SquidListenerPatch.PrepareAsync(before, check.Instance, check.Revision, check.Order, check.DesiredPort, ct);
            if (patch == null || Convert.ToHexString(SHA256.HashData(patch.Candidate)) != tree.CandidateHash) return Reject(Conflict);
            var instance = before.Instance;
            var graph = before.Graph!;
            var entry = instance.Entry!;
            var original = graph.Sources[entry];
            if (graph.Sources.Values.Any(file => string.IsNullOrWhiteSpace(file.Stamp))) return Reject(Conflict);
            var running = instance.State == SquidServiceState.Running;
            var auth = SquidDirectiveProjection.Create(graph).Authentication == SquidAuthenticationSource.NcsaFile;

            var revoked = false;
            async Task<bool> Current()
            {
                var latest = await host.ObserveAsync(ct);
                if (latest.Instance != instance || latest.Problem != null || latest.Graph?.Revision != check.Revision ||
                    !await host.ReadyAsync(intent, ct)) return false;
                if (journalStarted && journal.Recovery(intent) == null) return false;
                revoked = !await host.AuthorizedAsync(intent, ct);
                return !revoked && intent.ExpiresAt > clock.GetUtcNow() && !ct.IsCancellationRequested;
            }
            if (!await Current()) return Reject(revoked ? Denied : Conflict);
            if (running && !await VerifyAccessAsync(check.Instance, patch.PreviousPort, auth, ct)) return Reject(Invalid);
            if (!await Current()) return Reject(revoked ? Denied : Conflict);
            ct.ThrowIfCancellationRequested();
            journalStarted = true;
            journal.Begin(intent, instance, original);
            state = SquidCommitState.Unknown;
            var written = await host.ReplaceAsync(original, patch.Candidate, Current);
            if (written == null)
            {
                state = SquidCommitState.NotSubmitted;
                return Finish(revoked ? SquidPublishOutcome.Denied : SquidPublishOutcome.Conflict);
            }
            // Disconnects must not interrupt post-switch verification or guarded compensation.
            state = SquidCommitState.Published;
            async Task<bool> Matches(SquidSourceFile target, byte[] expected)
            {
                if (!target.Bytes.AsSpan().SequenceEqual(expected) || string.IsNullOrEmpty(target.Stamp)) return false;
                var live = await host.ObserveAsync(CancellationToken.None);
                if (live.Instance != instance || live.Problem != null || live.Graph is not { Revision: not null } actual ||
                    actual.Sources.Count != graph.Sources.Count || actual.Expansions.Count != graph.Expansions.Count) return false;
                foreach (var (path, input) in graph.Sources)
                {
                    var desired = path == entry ? target : input;
                    if (!actual.Sources.TryGetValue(path, out var current) || current.Identity != desired.Identity ||
                        current.Stamp != desired.Stamp || !current.Bytes.AsSpan().SequenceEqual(desired.Bytes)) return false;
                }
                return graph.Expansions.All(pair => actual.Expansions.TryGetValue(pair.Key, out var expanded) &&
                    expanded.SequenceEqual(pair.Value));
            }

            async Task<bool> Verify(SquidSourceFile target, byte[] bytes, int port)
            {
                if (!await Matches(target, bytes) || !await host.ValidateActiveAsync(instance) ||
                    !await Matches(target, bytes)) return false;
                if (!running) return true;
                return await host.ReloadAsync(instance) && await Matches(target, bytes) &&
                    await VerifyAccessAsync(check.Instance, port, auth, CancellationToken.None) && await Matches(target, bytes);
            }

            bool verified;
            try { verified = await Verify(written, patch.Candidate, patch.DesiredPort); }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException)
            { verified = false; }
            if (verified) return Finish(running ? SquidPublishOutcome.Verified : SquidPublishOutcome.ConfigurationOnly);
            if (!await Matches(written, patch.Candidate)) return new(state, SquidPublishOutcome.Reconcile);
            state = SquidCommitState.Unknown;
            var restored = await host.ReplaceAsync(written, original.Bytes, async () => journal.Recovery(intent) != null && await Matches(written, patch.Candidate));
            if (restored == null) return new(SquidCommitState.Published, SquidPublishOutcome.Reconcile);
            state = SquidCommitState.Restored;
            if (!await Verify(restored, original.Bytes, patch.PreviousPort)) return new(state, SquidPublishOutcome.Reconcile);
            return Finish(SquidPublishOutcome.Compensated);
        }
        catch (OperationCanceledException) when (!journalStarted && ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or
            OperationCanceledException or TimeoutException or System.Text.Json.JsonException)
        { return journalStarted ? new(state, SquidPublishOutcome.Reconcile) : Invalid; }
    }

    internal async Task<bool> VerifyRecoveryAsync(SquidListenerJournal.Image image,
        bool original, CancellationToken ct)
    {
        var instance = image.Instance;
        if (instance.Entry is not { } entry || instance.State is not (SquidServiceState.Running or SquidServiceState.Stopped)
            || !await host.ReadyAsync(image.Intent, ct)) return false;
        var live = await host.ObserveAsync(ct);
        var patch = await SquidListenerPatch.ReconstructAsync(live, image, ct);
        if (patch == null || Convert.ToHexString(SHA256.HashData(patch.Candidate)) != image.Intent.CandidateHash)
            return false;
        var graph = live.Graph!;
        var expected = original ? image.Original.Bytes : patch.Candidate;
        if (!graph.Sources[entry].Bytes.AsSpan().SequenceEqual(expected) ||
            graph.Sources.Values.Any(file => string.IsNullOrWhiteSpace(file.Stamp)) ||
            SquidValidationTree.Capture(live) is not { } tree ||
            await host.ParseAsync(tree, ct) != SquidParseOutcome.Accepted) return false;

        async Task<bool> Unchanged()
        {
            var now = await host.ObserveAsync(ct);
            return now.Instance == instance && now.Problem == null && now.Graph?.Revision == graph.Revision;
        }

        if (instance.State == SquidServiceState.Running)
        {
            if (!await Unchanged()) return false;
            var auth = SquidDirectiveProjection.Create(graph).Authentication == SquidAuthenticationSource.NcsaFile;
            var port = original ? patch.PreviousPort : patch.DesiredPort;
            if (!await VerifyAccessAsync(patch.Instance, port, auth, ct))
                return false;
        }
        return await host.ReadyAsync(image.Intent, ct) && await Unchanged();
    }

    private async Task<bool> VerifyAccessAsync(string instance, int port, bool auth, CancellationToken ct)
    {
        foreach (var trial in new[] { SquidTrial.Allow, SquidTrial.Deny, SquidTrial.Challenge })
        {
            if (!auth && trial == SquidTrial.Challenge) continue;
            var request = new SquidTrialRequest(Guid.NewGuid(), instance, port, trial);
            if (await host.ProbeAsync(request, ct) is not { } evidence || !evidence.Matches(request)) return false;
        }
        return true;
    }
}
