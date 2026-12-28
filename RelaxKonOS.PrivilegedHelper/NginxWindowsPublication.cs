using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;
using static RelaxKonOS.Protocol.Privileged.PrivilegedOperationKind;
using static RelaxKonOS.Protocol.WebServers.SiteChangeOutcome;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class NginxWindowsPublication
{
    private const string Marker = "pending";
    private sealed record Pending(string Actor, string RequestHash, string GrantStamp, NginxRecoveryImage Snapshot,
        uint? IndependentMaster);
    private sealed record Final(string Actor, string RequestHash, SiteChangeResult Result);
    private static string Receipt(Guid id) => id.ToString("N") + ".receipt";

    private static FileStream Lease()
    {
        VerifyPrivate(Recovery, true);
        var path = Path.Combine(Recovery, ".lock");
        if (File.Exists(path)) VerifyPrivate(path, false);
        return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void Retire(ProtectedHostJournal journal, Pending active)
    {
        var id = active.Snapshot.Operation;
        var committed = journal.Read<Final>(Receipt(id));
        if (committed == null || committed.Result.OperationId != id || active.Actor != committed.Actor ||
            active.RequestHash != committed.RequestHash) throw new IOException();
        File.Delete(Path.Combine(Recovery, Marker));
    }

    private static async Task<Grant> CurrentAsync(WindowsManagedRuntimePolicy runtimes, Pending active,
        bool original, CancellationToken ct, uint? replacement = null)
    {
        var snapshot = active.Snapshot;
        var issues = new HashSet<string>();
        var candidates = await NginxNativeInventory.WindowsCandidatesAsync(runtimes, issues, ct);
        if (issues.Count != 0 || candidates.Count != 1) throw new IOException();
        var (instance, configs) = candidates[0];
        if (replacement is { } pid)
            VerifyReplacement(active, candidates[0], pid);
        else if (instance.Stamp != snapshot.Graph.InstanceStamp ||
                 candidates[0].IndependentMaster != active.IndependentMaster) throw new IOException();

        // Compare the document graph with its original revision salt. The current launch
        // is independently verified above and never used to issue a replacement review.
        var graph = await new NginxConfigurationReader(configs, TimeProvider.System)
            .ReadGraphAsync(snapshot.Graph.InstanceStamp, instance.Entry, ct);
        var grant = await AuthorizeAsync(candidates[0], graph, runtimes, ct);
        if (grant.Stamp != active.GrantStamp || snapshot.Path != instance.Entry ||
            snapshot.Proof.Running != (grant.Master != null) ||
            graph.Revision != (original ? snapshot.Proof.GraphHash : snapshot.Graph.CandidateRevision) ||
            !(original ? snapshot.Proof.Matches(grant.Original) : snapshot.Proof.IsCandidate(grant.Original.Bytes)))
            throw new IOException();
        return grant;
    }

    private static async Task<SiteChangeResult> ApplyAsync(Guid id, WindowsManagedRuntimePolicy runtimes,
        NginxNativeCommand command, string scope, CancellationToken ct)
    {
        var hash = Hash(JsonSerializer.SerializeToUtf8Bytes(command));
        using var journal = Journal(true);
        using var lease = Lease();
        SiteChangeResult Outcome(SiteChangeOutcome result, bool? switched = false, bool? valid = null) =>
            new(id, result, result.ToString(), switched, valid, null, null, true);
        SiteChangeResult Finish(SiteChangeResult result, Pending? active = null)
        {
            result.OnDeserialized();
            var final = new Final(command.Actor, hash, result);
            journal.Create(Receipt(id), final);
            if (journal.Read<Final>(Receipt(id)) != final) throw new IOException();
            if (active != null) Retire(journal, active);
            return result;
        }

        if (journal.Read<Final>(Receipt(id)) is { } prior)
            return prior.Actor == command.Actor && prior.RequestHash == hash && prior.Result.OperationId == id
                ? prior.Result : Outcome(Conflict);
        if (journal.Read<Pending>(Marker) is { } running)
        {
            if (running.Snapshot.Operation == id)
                return running.Actor == command.Actor && running.RequestHash == hash
                    ? Outcome(RecoveryRequired, null) : Outcome(Conflict);
            if (journal.Read<Final>(Receipt(running.Snapshot.Operation)) == null) return Finish(Outcome(Conflict));
            Retire(journal, running);
        }
        Plan plan;
        try
        {
            plan = await EvaluateAsync(runtimes, command, scope, ct);
            if (!await ValidateAsync(plan.Grant, plan.Change.Patch.Candidate, ct))
                return Finish(Outcome(ValidationFailed, false, false));
            plan = await EvaluateAsync(runtimes, command, scope, ct);
        }
        catch (UnauthorizedAccessException) { return Finish(Outcome(Rejected)); }
        catch (Exception e) when (!ct.IsCancellationRequested && (NginxNativeInventory.Unavailable(e) || e is JsonException))
        { return Finish(Outcome(Conflict)); }

        using var materials = TlsFiles.Pin(plan.Grant, ct);
        using var live = plan.Grant.Master == null ? null : new Live(plan.Grant, plan.Change.Checks, ct);
        if (live != null && (live.Generation != plan.Worker || !await live.VerifyAsync(true, ct)))
            return Finish(Outcome(Conflict));
        var snapshot = new NginxRecoveryImage(id, NativeSiteProof.From(plan.Change), plan.Change.Patch.Origin.Path,
            plan.Grant.Original, plan.Change.Graph, DateTimeOffset.UtcNow);
        if (live != null && !live.AliveAtCapture(snapshot.CapturedAt)) return Finish(Outcome(Conflict));
        var pending = new Pending(command.Actor, hash, plan.Grant.Stamp, snapshot, plan.Grant.Master);
        journal.Create(Marker, pending);
        if (journal.Read<Pending>(Marker) is not { } saved ||
            !JsonSerializer.SerializeToUtf8Bytes(pending).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(saved)))
            throw new IOException();
        if (plan.Change.Preview.ExpiresAtUtc <= DateTimeOffset.UtcNow) return Finish(Outcome(Conflict), pending);
        if (live != null)
        {
            await CurrentAsync(runtimes, pending, true, ct);
            if (!await live.VerifyAsync(true, ct) || plan.Change.Preview.ExpiresAtUtc <= DateTimeOffset.UtcNow)
                return Finish(Outcome(Conflict), pending);
        }
        var result = await plan.Source.ExchangeWindowsAsync(snapshot, snapshot.Original, plan.Change.Patch.Candidate, false, ct);
        if (result == SiteExchange.Conflict) return Finish(Outcome(Conflict), pending);
        if (result != SiteExchange.Applied) return Outcome(RecoveryRequired, null);
        var written = await CurrentAsync(runtimes, pending, false, ct);
        var valid = await ValidateAsync(written, written.Original.Bytes, ct);
        if (valid)
        {
            written = await CurrentAsync(runtimes, pending, false, ct);
            if (live == null) return Finish(Outcome(DiskVerified, true, true), pending);
            if (!await live.ReloadAsync(written, ct)) return Outcome(RecoveryRequired, null);
            if (await live.VerifyAsync(false, ct))
            {
                await CurrentAsync(runtimes, pending, false, ct);
                return Finish(new(id, Verified, nameof(Verified), true, true, true, true, true), pending);
            }
        }
        written = await CurrentAsync(runtimes, pending, false, ct);
        if (live != null && !live.SameWorkers(ct)) return Outcome(RecoveryRequired, null);
        if (await plan.Source.ExchangeWindowsAsync(snapshot, written.Original, snapshot.Original.Bytes, true, ct) != SiteExchange.Applied)
            return Outcome(RecoveryRequired, null);
        var restored = await CurrentAsync(runtimes, pending, true, ct);
        if (!await ValidateAsync(restored, restored.Original.Bytes, ct)) return Outcome(RecoveryRequired, null);
        restored = await CurrentAsync(runtimes, pending, true, ct);
        if (live != null)
        {
            if ((valid && !await live.ReloadAsync(restored, ct)) || !await live.VerifyAsync(true, ct))
                return Outcome(RecoveryRequired, null);
            await CurrentAsync(runtimes, pending, true, ct);
            // Report the candidate's failed probe. The Restored outcome itself
            // requires a separate successful verification of the original routes.
            return Finish(new(id, Restored, nameof(Restored), true, valid, valid ? true : null, valid ? false : null, true), pending);
        }
        return Finish(Outcome(Restored, true, false), pending);
    }

    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
        WindowsManagedRuntimePolicy runtimes)
    {
        static PrivilegedOperationResult Invalid() => new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        if (!NginxPublicationRequest.Valid(request)) return Invalid();
        var id = request.OperationId!.Value;
        var command = request.NginxChange!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            if (request.Operation == NginxSiteReceipt)
            {
                // The admin may have provisioned an empty private directory before
                // the first write. A read must neither create the journal nor infer
                // an uncertain dispatch from the absence of any evidence.
                try { _ = File.GetAttributes(Recovery); }
                catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
                { return new(true); }
                VerifyPrivate(Recovery, true);
                if (!Directory.EnumerateFileSystemEntries(Recovery).Any()) return new(true);
                using var journal = Journal(false);
                if (journal.Read<Final>(Receipt(id)) is { } receipt && receipt.Actor == command.Actor &&
                    receipt.Result.OperationId == id) return new(true, NginxChangeResult: receipt.Result);
                if (journal.Read<Pending>(Marker) is { } active && active.Snapshot.Operation == id && active.Actor == command.Actor)
                    return new(true, NginxChangeResult: new(id, RecoveryRequired, "RecoveryRequired", null, null, null, null, true));
                return new(true);
            }
            if (request.Operation == NginxReviewSite)
            {
                var plan = await EvaluateAsync(runtimes, command, request.NginxScope!, timeout.Token);
                return new(true, NginxReview: plan.Change.Preview);
            }
            return new(true, NginxChangeResult: await ApplyAsync(id, runtimes, command, request.NginxScope!, timeout.Token));
        }
        catch (Exception e) when (NginxNativeInventory.Unavailable(e) || e is JsonException or CryptographicException)
        {
            if (request.Operation == NginxReviewSite) return Invalid();
            if (request.Operation == NginxSiteReceipt) return new(false, 78, ProblemCode: PrivilegedProblemCode.InternalError);
            return new(true, NginxChangeResult: new(id, Unconfirmed, "Unconfirmed", null, null, null, null, true));
        }
    }
}
