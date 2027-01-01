using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

internal sealed class TailscaleControlReviewChecks : ITailscaleNodeReader
{
    private TailscaleNodeSample node = new(TailscaleNodeState.Offline, TailscaleServiceState.Running,
        new string('A', 64), new("observed", "1.0", "Stopped", new("node", "host", "dns", [], false, false),
            [], TailnetName: "net", Account: new("user", "owner")), true, false);
    private TailscaleControlSnapshot control = new(new string('B', 64), false, true,
        true, Preferences: new(true, true, false, null, false, false, false, false));
    private readonly TailscaleLoginObservation login = new(new string('C', 64), new string('D', 64), "NeedsLogin", true);
    private Action? during;
    private int controls, logins;
    public Task<TailscaleNodeSample> ReadAsync(CancellationToken ct) => Task.FromResult(node);
    public Task<TailscaleControlSnapshot> ReadControlAsync(CancellationToken ct)
    {
        controls++;
        during?.Invoke();
        return Task.FromResult(control);
    }
    public Task<TailscaleLoginObservation> ReadLoginAsync(CancellationToken ct)
    {
        logins++;
        return Task.FromResult(login);
    }

    internal static async Task RunAsync()
    {
        var reader = new TailscaleControlReviewChecks();
        var scope = new ObservationScope("fixture", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "app", ObservationPolicy.Tailscale, null);
        var grant = new TailscaleReadGrant(scope, Guid.NewGuid(), true);
        var original = reader.node;
        var proof = new TailscaleAccessEvidence(original.Instance!, "management", "console", "restore",
            DateTimeOffset.UtcNow.AddMinutes(1));
        var evidence = proof;
        var allowed = true;
        var review = new TailscaleControlReview(reader, TimeProvider.System, (_, _) => Task.FromResult(allowed),
            (_, _, _) => Task.FromResult<TailscaleAccessEvidence?>(evidence));
        Task<TailscaleControlView> Read() => review.ReadAsync(grant, default);
        var view = await Read();
        var request = new TailscaleScopedPrepare(Guid.NewGuid(), view.ScopeRef!, view.Revision!, "connect");
        async Task<string> Require(TailscaleScopedPrepare r)
        {
            var prepared = await review.PrepareAsync(grant, r, default);
            return (await review.RevalidateAsync(grant, prepared, default)).Revision;
        }
        async Task Stale(TailscaleScopedPlan plan)
        {
            try { await review.RevalidateAsync(grant, plan, default); }
            catch (TailscaleControlException ex) when (ex.StatusCode == 409) { return; }
            throw new Exception("Altered or stale plan revalidated");
        }
        var prepared = await review.PrepareAsync(grant, request, default);
        TestAssert.Assert(prepared.ExpiresAt == proof.ValidUntil, "Plan exceeded recovery proof lifetime");
        await Stale(prepared with { Request = request with { OperationId = Guid.NewGuid() } });
        await Stale(prepared with { Request = request with { Action = "logout" } });
        await Stale(prepared with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) });
        await Stale(prepared with { ExpiresAt = prepared.ExpiresAt.AddSeconds(10) });
        async Task Reject(TailscaleScopedPrepare r, int code = 409)
        {
            try { await Require(r); }
            catch (TailscaleControlException ex) when (ex.StatusCode == code) { return; }
            catch (UnauthorizedAccessException) when (code == 403) { return; }
            throw new Exception("Unexpected Tailscale review acceptance");
        }
        TestAssert.Assert(await Require(request) == reader.control.Revision && reader.logins == 0,
            "Signed-in control did not recover its native revision");
        await Reject(request with { ScopeRef = "" }, 428);
        await Reject(request with { Action = "preferences" }, 400);
        await Reject(request with { Action = "login" });
        await Reject(request with { Action = "disconnect" });
        var current = grant;
        foreach (var other in new[] { scope with { SubjectId = Guid.NewGuid() }, scope with { SessionId = Guid.NewGuid() },
            scope with { WorkspaceId = Guid.NewGuid() }, scope with { DeviceId = Guid.NewGuid() },
            scope with { HostId = "other" }, scope with { AppId = "another" } })
        {
            grant = current with { Scope = other };
            await Reject(request);
        }
        grant = current with { Generation = Guid.NewGuid() };
        await Reject(request);
        grant = current with { Manage = false };
        await Reject(request, 403);
        grant = current;

        var status = original.Status!;
        foreach (var changed in new[] { status with { TailnetName = "other" }, status with { Account = new("other", "owner") },
            status with { Self = status.Self! with { Id = "new" } } })
        {
            reader.node = original with { Status = changed };
            await Reject(request);
        }
        reader.node = original with { Instance = new string('F', 64) };
        evidence = proof with { Instance = reader.node.Instance! };
        await Reject(request);
        reader.node = original;
        foreach (var bad in new[] { proof with { ManagementPath = "" }, proof with { IndependentConsole = proof.ManagementPath },
            proof with { RecoveryRevision = "other" }, proof with { ValidUntil = DateTimeOffset.UtcNow } })
        {
            evidence = bad;
            await Reject(request);
        }
        evidence = proof;
        var baseline = reader.control;
        reader.control = baseline with { Revision = new string('E', 64) };
        await Reject(request);
        reader.control = baseline;
        reader.during = () => reader.node = original with { Status = status with { TailnetName = "changed" } };
        await Reject(request);
        reader.node = original;
        reader.during = () => allowed = false;
        await Reject(request, 403);
        allowed = true;
        reader.during = null;
        reader.node = original with { Status = status with { Self = status.Self! with { LastSeen = DateTimeOffset.UtcNow } } };
        TestAssert.Assert(await Require(request) == baseline.Revision, "Volatile timestamp invalidated a stable node");
        var exit = new TailscalePeerDto("exit", "gateway", "gateway.test", ["100.64.1.2"], true, false, ExitNodeOption: true);
        reader.node = original with { Status = status with { Peers = [exit] } };
        var preference = request with { Action = "preferences", Preferences = baseline.Preferences! with { ExitNode = "100.64.1.2" } };
        var edit = await review.PrepareAsync(grant, preference, default);
        var approval = await review.RevalidateAsync(grant, edit, default);
        TestAssert.Assert(approval.ExitNodeFingerprint is { Length: 64 } &&
            approval.ExitNodeFingerprint == TailscaleExitNodeBinding.Resolve(reader.node, "100.64.1.2", DateTimeOffset.UtcNow) &&
            !System.Text.Json.JsonSerializer.Serialize(edit).Contains(approval.ExitNodeFingerprint),
            "Exit peer proof must remain private through revalidation");
        TestAssert.Assert(edit.PreviousPreferences == baseline.Preferences, "Missing previous preferences");
        await Stale(edit with { Request = preference with { Preferences = preference.Preferences! with { ShieldsUp = true } } });
        reader.node = original with { Status = status with { Peers = [exit with { Id = "new-owner" }] } };
        await Stale(edit);
        reader.node = original with { Status = status with { Peers = [exit, exit with { Id = "duplicate" }] } };
        await Reject(preference);
        await Reject(preference with { Preferences = preference.Preferences! with { ExitNode = "invalid" } }, 400);
        reader.node = original with { PeersComplete = false, Status = status with { Peers = null } };
        await Reject(request with { Action = "preferences", Preferences = baseline.Preferences });
        var controls = reader.controls;
        reader.node = original with { State = TailscaleNodeState.NeedsLogin, Status = new("observed", "1.0", "NeedsLogin"),
            PeersComplete = false };
        var signedOut = await Read();
        var signIn = request with { Action = "login", ScopeRef = signedOut.ScopeRef!, ExpectedRevision = signedOut.Revision! };
        TestAssert.Assert(signedOut.ScopeRef != view.ScopeRef && await Require(signIn) == reader.login.Revision &&
            reader.controls == controls, "Login did not bind the signed-out service");
        reader.node = reader.node with { PendingChallenge = true };
        await Reject(signIn);
        TestAssert.Assert(reader.logins == 3, "Pending challenge caused an extra login probe");
        Console.WriteLine("PASS Tailscale scoped control: owner, service, network, preferences, recovery, late change and login separation.");
    }
}
