using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.GatewayProxy;

internal sealed class SquidListenerTransactionChecks : ISquidListenerHost, ISquidSource
{
    private const string Entry = "/etc/squid/squid.conf";
    private const string Original = "http_port 127.0.0.1:3128 # keep\n" +
        "auth_param basic program /usr/lib/squid/basic_ncsa_auth /etc/squid/relaxkonos.passwd\n" +
        "acl users proxy_auth REQUIRED\nhttp_access allow users\nhttp_access deny all\n";
    private SquidSourceFile live = new("entry", Encoding.UTF8.GetBytes(Original), "initial");
    private SquidInstance instance = new(SquidServiceState.Running, Entry, new string('A', 64), "trusted");
    private readonly HashSet<Guid> nonces = [];
    private SquidPublishIntent? saved;
    private SquidPublishResult? receipt;
    private bool locked;
    private int writes, reloads;
    private string? fault;
    private readonly CancellationTokenSource disconnect = new();

    private sealed class Lease(Action release) : IDisposable { public void Dispose() => release(); }
    public Task<IDisposable> AcquireAsync(CancellationToken ct)
    {
        if (locked) throw new Exception("Concurrent publication");
        locked = true;
        return Task.FromResult<IDisposable>(new Lease(() => locked = false));
    }
    public Task<SquidPublishResult?> LookupAsync(SquidPublishIntent intent, CancellationToken ct) =>
        Task.FromResult(saved == null ? null : saved != intent ? new(SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict)
            : receipt ?? new SquidPublishResult(SquidCommitState.Unknown, SquidPublishOutcome.Reconcile));
    public Task<bool> AuthorizedAsync(SquidPublishIntent intent, CancellationToken ct) =>
        Task.FromResult(fault != "unauthorized" && !(fault == "revoked" && saved != null));
    public Task<bool> ReadyAsync(SquidPublishIntent intent, CancellationToken ct) => Task.FromResult(fault != "blocked");
    public Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct) =>
        Task.FromResult(path == Entry ? live with { Bytes = live.Bytes.ToArray() } : throw new IOException());
    public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct) => throw new Exception();
    public async Task<SquidObservation> ObserveAsync(CancellationToken ct) =>
        new(instance, await SquidNativeGraph.ObserveAsync(this, Entry, ct), null);
    public Task<SquidParseOutcome> ParseAsync(SquidValidationTree tree, CancellationToken ct)
    {
        if (!locked) throw new Exception("Unprotected parse");
        if (fault == "changed") live = live with { Identity = "other" };
        return Task.FromResult(fault == "parse" ? SquidParseOutcome.Rejected : SquidParseOutcome.Accepted);
    }
    public Task SaveIntentAsync(SquidPublishIntent intent, SquidSourceFile original, CancellationToken ct)
    {
        if (!locked || saved != null || !original.Bytes.SequenceEqual(live.Bytes)) throw new Exception("Bad recovery intent");
        if (fault == "journal") throw new IOException();
        saved = intent;
        return Task.CompletedTask;
    }
    public Task SaveResultAsync(SquidPublishIntent intent, SquidPublishResult result)
    {
        if (fault == "receipt") throw new IOException();
        receipt = result;
        return Task.CompletedTask;
    }
    public async Task<SquidSourceFile?> ReplaceAsync(SquidSourceFile expected, ReadOnlyMemory<byte> content, Func<Task<bool>> current)
    {
        if (!locked || saved == null) throw new Exception("Switch without intent");
        if (writes == 1 && fault == "late-drift") live = live with { Stamp = "external" };
        if (!await current() || live.Identity != expected.Identity || live.Stamp != expected.Stamp ||
            !live.Bytes.AsSpan().SequenceEqual(expected.Bytes)) return null;
        writes++;
        live = new("file-" + writes, content.ToArray(), "stamp-" + writes);
        if (fault == "disconnect") disconnect.Cancel();
        if (fault == "switch") throw new IOException();
        return live with { Bytes = live.Bytes.ToArray() };
    }
    public Task<bool> ValidateActiveAsync(SquidInstance expected) => Task.FromResult(fault != "invalid-live" || writes > 1);
    public Task<bool> ReloadAsync(SquidInstance expected)
    {
        reloads++;
        if (fault == "drift") live = live with { Identity = "external" };
        return Task.FromResult(fault != "reload" || writes > 1);
    }
    public Task<SquidTrialEvidence?> ProbeAsync(SquidTrialRequest request, CancellationToken ct)
    {
        if (!nonces.Add(request.Nonce) || request.Port != (writes == 1 ? 12345 : 3128) || request.Instance != instance.Identity)
            throw new Exception("Wrong Squid witness binding");
        var result = new SquidTrialEvidence(request, request.Trial switch
        {
            SquidTrial.Allow => 200,
            SquidTrial.Deny => 403,
            _ => 407
        }, true, request.Trial == SquidTrial.Allow, request.Trial == SquidTrial.Challenge);
        if (fault == "baseline" && writes == 0) return Task.FromResult<SquidTrialEvidence?>(null);
        if (writes == 1)
        {
            if (fault == "timeout") throw new TimeoutException();
            if (fault is "direct" or "late-drift" or "rollback") result = result with { ProxyWitness = false };
            if (fault == "deny" && request.Trial == SquidTrial.Deny) result = result with { OriginWitness = true };
            if (fault == "challenge" && request.Trial == SquidTrial.Challenge)
                result = result with { ProxyAuthenticationChallenge = false };
            if (fault == "replay") result = result with { Request = request with { Nonce = Guid.NewGuid() } };
        }
        if (writes == 2 && fault == "rollback") result = result with { Status = 500 };
        return Task.FromResult<SquidTrialEvidence?>(result);
    }

    internal static async Task RunAsync()
    {
        foreach (var scenario in new[] { "success", "stopped", "unauthorized", "blocked", "changed", "revoked",
            "baseline", "parse", "journal", "switch", "receipt", "disconnect", "reload", "drift", "late-drift",
            "direct", "deny", "challenge", "replay", "timeout", "invalid-live", "rollback", "hash", "expired" })
        {
            var host = new SquidListenerTransactionChecks { fault = scenario };
            using var lifetime = host.disconnect;
            if (scenario == "stopped") host.instance = host.instance with { State = SquidServiceState.Stopped };
            var graph = (await host.ObserveAsync(default)).Graph!;
            var candidate = Encoding.UTF8.GetBytes(Original.Replace(":3128", ":12345"));
            var intent = new SquidPublishIntent(Guid.NewGuid(), "owner",
                new(host.instance.Identity!, graph.Revision!, 1, 12345),
                scenario == "hash" ? new('F', 64) : Convert.ToHexString(SHA256.HashData(candidate)),
                DateTimeOffset.UtcNow.AddMinutes(scenario == "expired" ? -1 : 1));
            var transaction = new SquidListenerTransaction(host, TimeProvider.System);
            var result = await transaction.ApplyAsync(intent, lifetime.Token);
            var ok = scenario switch
            {
                "success" or "disconnect" => host.writes == 1 && host.reloads == 1 && host.nonces.Count == 6 &&
                    result is { Commit: SquidCommitState.Published, Outcome: SquidPublishOutcome.Verified },
                "stopped" => host.writes == 1 && host.reloads == 0 && host.nonces.Count == 0 &&
                    result.Outcome == SquidPublishOutcome.ConfigurationOnly,
                "revoked" or "unauthorized" => host.writes == 0 && result == new SquidPublishResult(
                    SquidCommitState.NotSubmitted, SquidPublishOutcome.Denied),
                "journal" => host.writes == 0 && result.Outcome == SquidPublishOutcome.Reconcile,
                "switch" => host.writes == 1 && result is { Commit: SquidCommitState.Unknown, Outcome: SquidPublishOutcome.Reconcile },
                "drift" or "late-drift" or "receipt" => host.writes == 1 &&
                    result is { Commit: SquidCommitState.Published, Outcome: SquidPublishOutcome.Reconcile },
                "rollback" => host.writes == 2 && result is { Commit: SquidCommitState.Restored, Outcome: SquidPublishOutcome.Reconcile },
                "direct" or "deny" or "challenge" or "replay" or "timeout" or "invalid-live" or "reload" =>
                    host.writes == 2 && host.nonces.Count >= 6 && Encoding.UTF8.GetString(host.live.Bytes) == Original &&
                    result is { Commit: SquidCommitState.Restored, Outcome: SquidPublishOutcome.Compensated },
                _ => host.writes == 0 && result.Commit == SquidCommitState.NotSubmitted
            };
            if (!ok || host.locked) throw new Exception($"Squid transaction {scenario} failed: {result}");
            if (host.saved == null) continue;
            var count = host.writes;
            var replay = await transaction.ApplyAsync(intent, default);
            var conflict = await transaction.ApplyAsync(intent with { Scope = "different" }, default);
            if (host.writes != count || host.receipt != null && scenario != "revoked" && replay != host.receipt ||
                conflict.Outcome is not (SquidPublishOutcome.Conflict or SquidPublishOutcome.Denied))
                throw new Exception("Squid intent replayed or crossed owners");
        }
        Console.WriteLine("PASS Squid conditional listener publication, probe evidence, drift and recovery (24 isolated scenarios).");
    }
}
