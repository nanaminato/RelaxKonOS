using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;
using static RelaxKonOS.Protocol.WebServers.SiteChangeOutcome;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class NginxNativePublication
{
    // Written only after both sides of renameat2 and the unchanged inputs were checked.
    // A matching body or file hash alone cannot establish which inode was exchanged.
    private sealed record ExchangeEvidence(Guid Id, string RequestHash, string GrantStamp, bool Original);
    private static string Evidence(Guid id, bool original) => id.ToString("N") + (original ? ".restored" : ".candidate");

    private static void RecordExchange(ProtectedHostJournal journal, Pending pending, Grant grant, bool original)
    {
        var proof = new ExchangeEvidence(pending.Id, pending.RequestHash, grant.Stamp, original);
        var name = Evidence(pending.Id, original);
        journal.Create(name, proof);
        Require(journal.Read<ExchangeEvidence>(name) == proof);
    }

    private static async Task<bool> InspectRecoveryAsync(ProtectedHostJournal journal, Pending pending,
        bool original, CancellationToken ct)
    {
        ExchangeEvidence? Read(bool restored)
        {
            var proof = journal.Read<ExchangeEvidence>(Evidence(pending.Id, restored));
            Require(proof == null || proof.Id == pending.Id && proof.RequestHash == pending.RequestHash
                && proof.Original == restored && IsDigest(proof.GrantStamp));
            return proof;
        }
        var exchanged = Read(false);
        var restored = Read(true);
        Require(restored == null || exchanged != null);
        Require(original == (exchanged == null || restored != null));
        var stamp = (restored ?? exchanged)?.GrantStamp ?? pending.InitialGrant;
        var configs = new NginxDirectorySource([Root]);
        var issues = new HashSet<string>();
        var instances = await NginxNativeInventory.DiscoverAsync(configs, issues, ct);
        Require(issues.Count == 0 && instances.Length == 1 && instances[0].Stamp == pending.InstanceStamp);
        var instance = instances[0];
        var reader = new NginxConfigurationReader(configs, TimeProvider.System);
        async Task<(Inspection Site, string Revision, byte[] Bytes)> InspectCurrentAsync()
        {
            var graph = await reader.ReadGraphAsync(instance.Stamp, Entry, ct);
            var grant = Authorize(instance, graph, pending.Kind, ct);
            Require(graph.Revision != null && grant.Stamp == stamp &&
                Root + "/conf.d/" + grant.Policy.Target == pending.Target);
            var image = await configs.CaptureAsync(pending.Target, ct);
            Require(image.Security == pending.Original.Security &&
                (original ? image.Bytes.AsSpan().SequenceEqual(pending.Original.Bytes) : Hash(image.Bytes) == pending.CandidateHash));
            if (exchanged == null)
                Require(graph.Revision == pending.Revision && image.Identity == pending.Original.Identity
                    && image.PathStamp == pending.Original.PathStamp);
            Require(Stamp(pending.Target, ct) == grant.Inputs[pending.Target]);
            return (new(grant, instance, configs), graph.Revision, image.Bytes);
        }

        // OwnerAsync checks the unit's running/stopped state, invocation and sockets.
        // Refuse a queued service action too, even when the master is still active.
        async Task<int> QuiescentOwnerAsync(Inspection site)
        {
            var pid = await OwnerAsync(site, ct);
            var job = await CommandAsync(Systemctl, ["show", "-p", "Job", "--all", Unit], ct);
            Require(job.Trim() == "Job=");
            return pid;
        }

        var before = await InspectCurrentAsync();
        var pid = await QuiescentOwnerAsync(before.Site);
        var workers = pid == 0 ? [] : Workers(pid);
        Require(await ValidateAsync(before.Site, before.Bytes, before.Bytes, ct));
        // Fresh authorization describes the CURRENT routing as its before-state.
        if (pid != 0)
            Require(workers.Count > 0 && await ProbeAsync(before.Site, true, pid, ct));
        var after = await InspectCurrentAsync();
        Require(after.Revision == before.Revision && await QuiescentOwnerAsync(after.Site) == pid
            && (pid == 0 || workers.SetEquals(Workers(pid))));
        return pid != 0;
    }

    // Local administration only. No mutation of Nginx files, reload or request replay.
    internal static async Task<int> ReconcileAsync(string[] args)
    {
        if (new LinuxUnixSocketFileSystem().EffectiveUserId != 0) return 77;
        var lookup = args is ["pending"];
        Guid id = default;
        if (!lookup && (args is not [var operation, "candidate" or "original"] ||
            !Guid.TryParseExact(operation, "D", out id) || id == Guid.Empty)) return 64;
        try
        {
            using var lease = Lease();
            using var journal = Journal(false);
            var pending = journal.Read<Pending>(Marker);
            if (lookup)
            {
                if (pending == null) return 66;
                Console.WriteLine(pending.Id.ToString("D"));
                return 0;
            }
            bool original = args[1] == "original";
            var outcome = original ? ReconciledOriginal : ReconciledCandidate;
            var prior = journal.Read<Final>(Receipt(id));
            if (prior != null)
            {
                Require(prior.Result.OperationId == id && prior.Result.Outcome == outcome);
                if (pending?.Id == id) Retire(journal);
                return 0;
            }
            Require(pending != null && pending.Id == id);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var running = await InspectRecoveryAsync(journal, pending, original, timeout.Token);
            Require(journal.Read<Pending>(Marker) is { } latest && Digest(latest) == Digest(pending));
            var result = new SiteChangeResult(id, outcome, outcome.ToString(), null, true, null, running ? true : null, true);
            result.OnDeserialized();
            var final = new Final(pending.Actor, pending.RequestHash, result);
            journal.Create(Receipt(id), final);
            Require(journal.Read<Final>(Receipt(id)) == final);
            Retire(journal);
            return 0;
        }
        catch (Exception error) when (NginxNativeInventory.Unavailable(error) ||
            error is JsonException or CryptographicException or TimeoutException)
        {
            return 78;
        }
    }
}
