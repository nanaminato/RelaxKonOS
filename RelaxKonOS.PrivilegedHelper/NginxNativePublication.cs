using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;
using static RelaxKonOS.Protocol.Privileged.PrivilegedOperationKind;
using static RelaxKonOS.Protocol.WebServers.SiteChangeOutcome;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class NginxNativePublication
{
    private sealed record Pending(Guid Id, string Actor, string RequestHash, string Target,
        NginxFileImage Original, string CandidateHash, string Revision, string InstanceStamp,
        NginxStaticEdit Kind, string InitialGrant);
    private sealed record Final(string Actor, string RequestHash, SiteChangeResult Result);
    private const string Marker = "pending";
    private static string Receipt(Guid id) => id.ToString("N") + ".receipt";

    private static FileStream Lease()
    {
        const string path = "/var/lib/relaxkonos-nginx.lock";
        using var parent = Open("/var/lib", true, default);
        try { using var prior = Open(path, false, default); }
        catch (FileNotFoundException) { }
        var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        try
        {
            var stamp = Inspect(file.SafeFileHandle, false);
            Require((stamp.Mode & 0xfff) == 0x180);
            Recheck(path, file.SafeFileHandle, false, stamp.Stamp, default);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static ProtectedHostJournal Journal(bool create)
    {
        if (create)
        {
            using var parent = Open("/var/lib", true, default);
            Directory.CreateDirectory(Recovery, (UnixFileMode)0x1c0);
            LinuxDirectorySync.Flush("/var/lib");
        }
        using var root = Open(Recovery, true, default);
        var id = Inspect(root, true).Identity;
        void Check()
        {
            using var directory = Open(Recovery, true, default);
            var info = Inspect(directory, true);
            Require(info.Identity == id && (info.Mode & 0xfff) == 0x1c0);
        }
        static void Verify(string path)
        {
            using var handle = Open(path, false, default);
            Require((Inspect(handle, false).Mode & 0xfff) == 0x180);
        }
        Check();
        const string path = Recovery + "/.journal.key";
        try { Verify(path); }
        catch (FileNotFoundException) when (create) { }
        var key = create ? ProtectedHostJournal.LoadOrCreateKey(path, verifyRoot: Check) : ProtectedHostJournal.LoadKey(path);
        try
        {
            Verify(path);
            Check();
            return new("RelaxKonOS/Nginx/site/v1/", Recovery, key, Check, Verify);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void Retire(ProtectedHostJournal journal)
    {
        if (journal.Read<Pending>(Marker) is not { } pending) return;
        if (journal.Read<Final>(Receipt(pending.Id)) is not { } final || final.Actor != pending.Actor
            || final.RequestHash != pending.RequestHash || final.Result.OperationId != pending.Id
            || final.Result.Outcome is not (Verified or DiskVerified or Restored or ReconciledCandidate or ReconciledOriginal)) throw new IOException();
        File.Delete(Recovery + "/" + Evidence(pending.Id, false));
        File.Delete(Recovery + "/" + Evidence(pending.Id, true));
        File.Delete(Recovery + "/" + Marker);
        LinuxDirectorySync.Flush(Recovery);
    }

    private static async Task<SiteChangeResult> ApplyAsync(Guid id, string scope, NginxNativeCommand command,
        CancellationToken ct)
    {
        string hash = Digest(command);
        using var lease = Lease();
        using var journal = Journal(true);
        if (journal.Read<Final>(Receipt(id)) is { } prior)
            return prior.Actor == command.Actor && prior.RequestHash == hash && prior.Result.OperationId == id
                ? prior.Result : new(id, Conflict, "Conflict", false, null, null, null, true);
        SiteChangeResult Finish(SiteChangeResult result)
        {
            result.OnDeserialized();
            var final = new Final(command.Actor, hash, result);
            journal.Create(Receipt(id), final);
            if (journal.Read<Final>(Receipt(id)) != final) throw new IOException();
            if (result.Outcome is Verified or Restored or DiskVerified) Retire(journal);
            return result;
        }

        if (journal.Read<Pending>(Marker) is { } active)
        {
            if (active.Id == id)
                return active.Actor == command.Actor && active.RequestHash == hash
                    ? new(id, RecoveryRequired, "RecoveryRequired", null, null, null, null, true)
                    : new(id, Conflict, "Conflict", false, null, null, null, true);
            // The lease proves that the new operation has not been dispatched. Persist
            // its rejection without retiring the interrupted operation or its evidence.
            if (journal.Read<Final>(Receipt(active.Id)) == null)
                return Finish(new(id, Conflict, "Conflict", false, null, null, null, true));
            Retire(journal);
        }

        Plan plan;
        int pid;
        try
        {
            plan = await EvaluateAsync(command, scope, ct);
            // No exchange has been dispatched. A failed listener ownership
            // check must stay rejected even if the competing socket goes away.
            pid = await OwnerAsync(plan, ct);
        }
        catch (InvalidOperationException)
        { return Finish(new(id, Conflict, "Conflict", false, null, null, null, true)); }
        catch (UnauthorizedAccessException)
        { return Finish(new(id, Rejected, "Rejected", false, null, null, null, true)); }
        var candidate = plan.Change.Patch.Candidate.ToArray();
        var original = plan.Original.Bytes;
        if (!await ValidateAsync(plan, original, candidate, ct)
            || pid != 0 && !await ProbeAsync(plan, true, pid, ct))
            return Finish(new(id, ValidationFailed, "ValidationFailed", false, false, null, null, true));
        plan = await EvaluateAsync(command, scope, ct);
        if (!candidate.AsSpan().SequenceEqual(plan.Change.Patch.Candidate.Span)
            || !original.AsSpan().SequenceEqual(plan.Original.Bytes)) throw new IOException();
        var path = plan.Change.Patch.Origin.Path;
        journal.Create(Marker, new Pending(id, command.Actor, hash, path, plan.Original,
            Hash(candidate), plan.Change.GraphRevision, plan.Instance.Stamp, plan.Grant.Kind, plan.Grant.Stamp));
        var pending = journal.Read<Pending>(Marker);
        Require(pending?.Id == id && pending.Actor == command.Actor && pending.RequestHash == hash
            && pending.Original.Bytes.AsSpan().SequenceEqual(original) && pending.CandidateHash == Hash(candidate));
        var written = await SwapAsync(plan, plan.Original, candidate, plan.Grant.Inputs[path], pid, ct);
        var live = await StableAsync(plan, written, ct);
        Require(live.Current == plan.Grant.Next);
        RecordExchange(journal, pending!, live, false);
        var valid = await ValidateAsync(plan, candidate, candidate, ct);
        bool? reloaded = null, probed = null;
        async Task<HashSet<(int Pid, ulong Start)>> Reload(NginxFileImage expected)
        {
            Require(await OwnerAsync(plan, ct) == pid);
            await StableAsync(plan, expected, ct);
            var previous = Workers(pid);
            Require(previous.Count > 0);
            await CommandAsync(Systemctl, ["reload", Unit], ct);
            Require(await OwnerAsync(plan, ct) == pid);
            return previous;
        }
        if (valid)
        {
            if (pid == 0)
            {
                Require(await OwnerAsync(plan, ct) == 0);
                await StableAsync(plan, written, ct);
                return Finish(new(id, DiskVerified, "DiskVerified", true, true, null, null, true));
            }
            var previous = await Reload(written);
            reloaded = true;
            probed = await ProbeAsync(plan, false, pid, ct, previous);
            if (probed == true)
            {
                await StableAsync(plan, written, ct);
                return Finish(new(id, Verified, "Verified", true, true, true, true, true));
            }
        }
        var restored = await SwapAsync(plan, written, original, live.Inputs[path], pid, ct);
        var rollback = await StableAsync(plan, restored, ct);
        Require(rollback.Current == plan.Grant.Current);
        RecordExchange(journal, pending!, rollback, true);
        Require(await ValidateAsync(plan, original, original, ct));
        if (pid != 0)
        {
            var previous = await Reload(restored);
            Require(await ProbeAsync(plan, true, pid, ct, previous));
        }
        await StableAsync(plan, restored, ct);
        return Finish(new(id, Restored, "Restored", true, valid, reloaded, probed, true));
    }

    internal static async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request)
    {
        static PrivilegedOperationResult Invalid() => new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        if (!OperatingSystem.IsLinux() || !NginxPublicationRequest.Valid(request)) return Invalid();
        var id = request.OperationId!.Value;
        var command = request.NginxChange!;
        var query = request.Operation == NginxSiteReceipt;
        var preview = request.Operation == NginxReviewSite;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            if (query)
            {
                using var journal = Journal(false);
                if (journal.Read<Final>(Receipt(id)) is { } receipt
                    && receipt.Actor == command.Actor && receipt.Result.OperationId == id)
                    return new(true, NginxChangeResult: receipt.Result);
                if (journal.Read<Pending>(Marker) is { } pending && pending.Id == id && pending.Actor == command.Actor)
                    return new(true, NginxChangeResult: new(id, RecoveryRequired, "RecoveryRequired", null, null, null, null, true));
                return new(true);
            }
            if (preview)
            {
                var plan = await EvaluateAsync(command, request.NginxScope!, timeout.Token);
                return new(true, NginxReview: plan.Change.Preview);
            }
            return new(true, NginxChangeResult: await ApplyAsync(id, request.NginxScope!, command, timeout.Token));
        }
        catch (FileNotFoundException) when (query && !Directory.Exists(Recovery)) { return new(true); }
        catch (Exception e) when (NginxNativeInventory.Unavailable(e) || e is JsonException or CryptographicException)
        {
            return preview ? Invalid() : new(true, NginxChangeResult: new(id, Unconfirmed, "Unconfirmed", null, null, null, null, true));
        }
    }
}

internal static class NginxPublicationRequest
{
    internal static bool Valid(PrivilegedOperationRequest request)
    {
        static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
        if (request.OperationId is not Guid id || id == Guid.Empty
            || request.Correlation?.IsValid() != true || request.Correlation.OperationId != id
            || request.Correlation.Action != "privileged.operation" || request.NginxChange is not { } command
            || !IsDigest(command.Actor) || request != new PrivilegedOperationRequest(request.Operation,
                OperationId: id, Correlation: request.Correlation, NginxChange: command, NginxScope: request.NginxScope))
            return false;
        var query = request.Operation == NginxSiteReceipt;
        var preview = request.Operation == NginxReviewSite;
        if (query ? request.NginxScope != null || command != new NginxNativeCommand(command.Actor)
            : !IsDigest(request.NginxScope) || command.InstanceRef is not { Length: 67 } instance
                || !instance.StartsWith("ni_", StringComparison.Ordinal) || !IsDigest(instance[3..])
                || command.Intent?.IsValid() != true || (preview ? command.ReviewId != null
                    : request.Operation != NginxPublishSite || command.ReviewId is not { Length: 83 })) return false;
        return true;
    }
}
