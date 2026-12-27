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
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private string receiptName = "";
    private byte[]? savedImage;
    private bool Started => File.Exists(Path.Combine(directory.FullName, "pending"));
    public SquidListenerJournal OpenJournal() => new(directory.FullName, key, () => { });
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
    public Task<bool> AuthorizedAsync(SquidPublishIntent intent, CancellationToken ct) =>
        Task.FromResult(fault != "unauthorized" && !(fault == "revoked" && Started));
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
    public async Task<SquidSourceFile?> ReplaceAsync(SquidSourceFile expected, ReadOnlyMemory<byte> content, Func<Task<bool>> current)
    {
        if (!locked || !Started) throw new Exception("Switch without intent");
        if (fault == "success") savedImage = File.ReadAllBytes(Path.Combine(directory.FullName, "pending"));
        if (fault == "lost-image") File.Delete(Path.Combine(directory.FullName, "pending"));
        if (writes == 1 && fault == "late-drift") live = live with { Stamp = "external" };
        if (!await current() || live.Identity != expected.Identity || live.Stamp != expected.Stamp ||
            !live.Bytes.AsSpan().SequenceEqual(expected.Bytes)) return null;
        writes++;
        live = new("file-" + writes, content.ToArray(), "stamp-" + writes);
        if (fault == "disconnect") disconnect.Cancel();
        if (fault == "receipt") File.WriteAllBytes(Path.Combine(directory.FullName, receiptName), []);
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
        foreach (var stopped in new[] { false, true })
        foreach (var original in new[] { false, true })
        {
            var host = new SquidListenerTransactionChecks();
            try { await host.ReconcileAsync(original, stopped); }
            finally { host.directory.Delete(true); }
        }
        Console.WriteLine("PASS Squid host reconciliation validates both configurations in running and stopped states.");
        foreach (var scenario in new[] { "success", "stopped", "unauthorized", "blocked", "changed", "revoked",
            "baseline", "parse", "journal", "lost-image", "switch", "receipt", "disconnect", "reload", "drift", "late-drift",
            "direct", "deny", "challenge", "replay", "timeout", "invalid-live", "rollback", "hash", "expired" })
        {
            var host = new SquidListenerTransactionChecks { fault = scenario };
            try { await host.RunScenarioAsync(scenario); }
            finally { host.directory.Delete(true); }
        }
        Console.WriteLine("PASS Squid conditional listener publication, protected recovery and replay (25 isolated scenarios).");
    }

    private async Task ReconcileAsync(bool original, bool stopped)
    {
        using var lifetime = disconnect;
        using var lease = await AcquireAsync(default);
        if (stopped) instance = instance with { State = SquidServiceState.Stopped };
        var graph = (await ObserveAsync(default)).Graph!;
        var candidate = Encoding.UTF8.GetBytes(Original.Replace(":3128", ":12345"));
        using var journal = OpenJournal();
        var intent = journal.Reserve("owner", new(instance.Identity!, graph.Revision!, 1, 12345),
            Convert.ToHexString(SHA256.HashData(candidate)), DateTimeOffset.UtcNow.AddMinutes(1));
        journal.Begin(intent, instance, live);
        var image = journal.PendingImage()!;
        writes = original ? 2 : 1;
        live = new("current", original ? live.Bytes : candidate, "after-switch");
        var snapshot = live;
        Task<bool> Verify(bool restore) => new SquidListenerTransaction(this, TimeProvider.System).VerifyRecoveryAsync(image, restore, default);
        if (await Verify(!original)) throw new Exception("Wrong administrator decision accepted");
        foreach (var issue in new[] { "blocked", "parse", "changed" })
        {
            fault = issue;
            if (await Verify(original)) throw new Exception("Accepted reconciliation with " + issue);
            live = snapshot;
        }
        if (!stopped && !original)
        {
            fault = "challenge";
            if (await Verify(false)) throw new Exception("Unconfirmed proxy challenge accepted");
        }
        fault = null;
        live = live with { Bytes = [.. live.Bytes, 10] };
        if (await Verify(original)) throw new Exception("Changed entry accepted");
        live = snapshot;
        if (!await Verify(original) || reloads != 0 || writes != (original ? 2 : 1) || !Started ||
            stopped && nonces.Count != 0) throw new Exception("Reconciliation changed the native host");
        var result = original
            ? new SquidPublishResult(SquidCommitState.Restored, SquidPublishOutcome.ReconciledOriginal)
            : new SquidPublishResult(SquidCommitState.Published, SquidPublishOutcome.ReconciledCandidate);
        result.OnDeserialized();
        journal.Finish(intent, result);
        using var reopened = OpenJournal();
        if (!reopened.AlreadyReconciled(intent.OperationId, result) || Started ||
            reopened.Query("owner", intent.OperationId) != result || reopened.Query("other", intent.OperationId) == result)
            throw new Exception("Reconciled receipt lost its scope or was not durable");
    }

    private async Task RunScenarioAsync(string scenario)
    {
        using var lifetime = disconnect;
        if (scenario == "stopped") instance = instance with { State = SquidServiceState.Stopped };
        var graph = (await ObserveAsync(default)).Graph!;
        var candidate = Encoding.UTF8.GetBytes(Original.Replace(":3128", ":12345"));
        using var journal = OpenJournal();
        var intent = journal.Reserve("owner",
            new(instance.Identity!, graph.Revision!, 1, 12345),
            scenario == "hash" ? new('F', 64) : Convert.ToHexString(SHA256.HashData(candidate)),
            DateTimeOffset.UtcNow.AddMinutes(scenario == "expired" ? -1 : 1));
        receiptName = $"{intent.OperationId:N}.receipt";
        if (scenario == "journal") File.Delete(Path.Combine(directory.FullName, $"{intent.OperationId:N}.permit"));
        var transaction = new SquidListenerTransaction(this, TimeProvider.System);
        var result = await transaction.ApplyAsync(intent, lifetime.Token);
        var ok = scenario switch
        {
            "success" or "disconnect" => writes == 1 && reloads == 1 && nonces.Count == 6 &&
                result is { Commit: SquidCommitState.Published, Outcome: SquidPublishOutcome.Verified },
            "stopped" => writes == 1 && reloads == 0 && nonces.Count == 0 &&
                result.Outcome == SquidPublishOutcome.ConfigurationOnly,
            "revoked" or "unauthorized" => writes == 0 && result == new SquidPublishResult(
                SquidCommitState.NotSubmitted, SquidPublishOutcome.Denied),
            "journal" or "lost-image" => writes == 0 && result.Outcome == SquidPublishOutcome.Reconcile,
            "switch" => writes == 1 && result is { Commit: SquidCommitState.Unknown, Outcome: SquidPublishOutcome.Reconcile },
            "drift" or "late-drift" or "receipt" => writes == 1 &&
                result is { Commit: SquidCommitState.Published, Outcome: SquidPublishOutcome.Reconcile },
            "rollback" => writes == 2 && result is { Commit: SquidCommitState.Restored, Outcome: SquidPublishOutcome.Reconcile },
            "direct" or "deny" or "challenge" or "replay" or "timeout" or "invalid-live" or "reload" =>
                writes == 2 && nonces.Count >= 6 && Encoding.UTF8.GetString(live.Bytes) == Original &&
                result is { Commit: SquidCommitState.Restored, Outcome: SquidPublishOutcome.Compensated },
            _ => writes == 0 && result.Commit == SquidCommitState.NotSubmitted
        };
        if (!ok || locked) throw new Exception($"Squid transaction {scenario} failed: {result}");
        if (writes == 0 && scenario != "revoked")
        {
            if (scenario is "baseline" or "blocked" or "changed" or "parse" or "hash" or "expired")
            {
                fault = null;
                if (journal.Query(intent.Scope, intent.OperationId) != result ||
                    await transaction.ApplyAsync(intent, default, reserve: true) != result || writes != 0)
                    throw new Exception("A refused publication became executable");
            }
            return;
        }
        var count = writes;
        using var reopened = OpenJournal();
        var replay = await transaction.ApplyAsync(intent, default);
        if (replay != reopened.Lookup(intent) || writes != count ||
            reopened.Lookup(intent with { Scope = "different" })?.Outcome != SquidPublishOutcome.Reconcile ||
            reopened.Lookup(intent with { Check = intent.Check with { DesiredPort = 12346 } })?.Outcome != SquidPublishOutcome.Reconcile)
            throw new Exception("Squid operation replayed or crossed owners");
        if (result.Outcome == SquidPublishOutcome.Reconcile)
        {
            var image = reopened.Recovery(intent);
            if (image == null || image.Instance != instance || Encoding.UTF8.GetString(image.Original.Bytes) != Original ||
                replay.Outcome != SquidPublishOutcome.Reconcile || reopened.Recovery(intent with { Scope = "other" }) != null)
                throw new Exception("Squid recovery lost");
            try { reopened.Reserve(intent.Scope, intent.Check, intent.CandidateHash, intent.ExpiresAt); throw new Exception("Pending bypass"); }
            catch (IOException) { }
        }
        else if (replay != result || Started || reopened.Query(intent.Scope, intent.OperationId) != result ||
            reopened.Query("other", intent.OperationId).Outcome != SquidPublishOutcome.Reconcile) throw new Exception("Squid receipt lost");
        foreach (var file in directory.GetFiles())
            if (Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName)).Contains("http_port"))
                throw new Exception("Unprotected recovery");
        if (scenario == "success")
        {
            using var wrong = new SquidListenerJournal(directory.FullName, RandomNumberGenerator.GetBytes(32), () => { });
            if (wrong.Lookup(intent)?.Outcome != SquidPublishOutcome.Reconcile) throw new Exception("Wrong key accepted");
            var path = Path.Combine(directory.FullName, receiptName);
            // Recover the exact bytes present between receipt fsync and pending unlink.
            var pending = Path.Combine(directory.FullName, "pending");
            var permit = Path.Combine(directory.FullName, $"{intent.OperationId:N}.permit");
            var receipt = File.ReadAllBytes(path);
            File.WriteAllBytes(pending, savedImage!);
            if (reopened.PendingIntent("other") != null || reopened.PendingIntent(intent.Scope) != intent ||
                await transaction.ApplyAsync(intent, default) != result || !Started || writes != count)
                throw new Exception("Replay changed pending state");
            void MustStayBlocked(SquidListenerJournal store)
            {
                try { store.Reserve("next", intent.Check, intent.CandidateHash, intent.ExpiresAt); throw new Exception("Unverified retirement"); }
                catch (IOException) { }
                if (!Started) throw new Exception("Recovery image removed");
            }
            MustStayBlocked(wrong);
            File.WriteAllBytes(permit, receipt);
            MustStayBlocked(reopened);
            File.Delete(permit);
            File.Delete(path);
            MustStayBlocked(reopened);
            File.WriteAllBytes(path, savedImage!);
            MustStayBlocked(reopened);
            File.WriteAllBytes(path, receipt);
            var next = reopened.Reserve("next", intent.Check, intent.CandidateHash, intent.ExpiresAt);
            if (Started || reopened.Lookup(next) != null || reopened.Query(intent.Scope, intent.OperationId) != result)
                throw new Exception("Durable terminal did not release the writer");
            live = new("entry", Encoding.UTF8.GetBytes(Original), "initial");
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(80));
            if ((await transaction.ApplyAsync(intent, default)).Outcome != SquidPublishOutcome.Reconcile)
                throw new Exception("Corrupt receipt accepted");
            File.Delete(path);
            if ((await transaction.ApplyAsync(intent, default)).Outcome != SquidPublishOutcome.Reconcile || writes != count)
                throw new Exception("Missing receipt replayed");
        }
    }
}
